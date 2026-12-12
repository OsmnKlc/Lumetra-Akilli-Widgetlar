(function () {
  'use strict';
  var $ = function (id) { return document.getElementById(id); };
  var host = window.chrome && window.chrome.webview;
  function post(m) { if (host) host.postMessage(m); }
  function act(verb, a) { post('act:' + verb + ':' + JSON.stringify(a || {})); }
  function esc(s) { return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]; }); }
  var NOTE_EDGE = 'Kapatma: Edge çekirdeği (WebView2) widget\'ların ve birçok uygulamanın internetini kullanır';
  var NOTE_PROT = 'Korunuyor: widget\'lar bunu kullanır';
  function exeName(path) { return String(path || '').replace(/\//g, '\\').split('\\').pop().toLowerCase(); }
  function isEdgeApp(c) { return exeName(c && c.path) === 'msedge.exe'; }
  function appHint(c) { return (c && c.prot) ? NOTE_PROT : (isEdgeApp(c) ? NOTE_EDGE : ''); }
  function gb(b) { if (b == null || b < 0) return '–'; var g = b / 1073741824; return g >= 1 ? (g >= 100 ? Math.round(g) : g.toFixed(1).replace('.', ',')) + ' GB' : Math.round(b / 1048576) + ' MB'; }
  function base(p) { return String(p || '').split('\\').pop(); }
  var cfg = { expanded: false, tab: 'guv', maint: false }, sec = null, sto = null, progQ = '', busy = {};
  var detail = false; // gs2 summary vs. full detail ("Tümü")

  // ---------------- height / window
  var lastH = 0;
  function reportH() {
    // open state is the fixed gs2 size: 414px glass (+8px transparent margin each side = 430px window)
    var h = cfg.expanded ? 414 : Math.ceil($('card').querySelector('.inner').getBoundingClientRect().height + ($('msg').classList.contains('hide') ? 0 : 34));
    if (h !== lastH) { lastH = h; post('h:' + h); }
    document.documentElement.classList.toggle('scroll', !cfg.expanded && h > window.innerHeight + 2);
  }
  new ResizeObserver(reportH).observe($('card').querySelector('.inner'));
  window.addEventListener('resize', reportH);
  $('grab').addEventListener('mousedown', function (e) { if (e.button === 0) post('grab'); });
  // posfix: settings (gear) = position edit mode; only then can the card be dragged (host ignores 'grab' otherwise)
  var editing = false;
  var editT = 0;
  // hotfix-1212: edit mode used to stay on forever (only a 1px edge hint) and swallowed the ">" / tab clicks. It now ends by itself after 30 s.
  window.__setEdit = function (on) { editing = !!on; document.documentElement.classList.toggle('editing', editing); clearTimeout(editT); if (editing) editT = setTimeout(function () { if (editing) { window.__setEdit(false); post('edit:off'); } }, 30000); };
  function togEdit(e) { if (e) e.stopPropagation(); window.__setEdit(!editing); post(editing ? 'edit:on' : 'edit:off'); }
  $('pos').addEventListener('click', togEdit);
  $('card').addEventListener('mousedown', function (e) {
    if (!editing || e.button !== 0 || e.target.closest('#pos, #pos-mini, #chev, #refresh, #htabs')) return;   // hotfix-1212: header buttons / tabs are never a drag handle
    if (e.target.closest('#grab, #collapsed')) return;   // these already post 'grab'
    e.preventDefault(); post('grab');
  }, true);
  $('chev').addEventListener('click', function () { cfg.expanded = !cfg.expanded; post('exp:' + (cfg.expanded ? 1 : 0)); layout(); });
  $('refresh').addEventListener('click', function () { this.classList.add('spin'); var m = $('refresh-mini'); if (m) m.classList.add('spin'); var t = this; setTimeout(function () { t.classList.remove('spin'); if (m) m.classList.remove('spin'); }, 1500); post('exp:' + (cfg.expanded ? 1 : 0)); act('battery'); });
  ['guv', 'dep'].forEach(function (t) { $('tab-' + t).addEventListener('click', function () { cfg.tab = t; detail = false; post('tab:' + t); layout(); }); });
  var SEC_IDS = { 'Windows güncellemesi': 'sec-wu', 'Sürücü güncelleme': 'sec-drv', 'Windows Defender': 'sec-def', 'Güvenlik duvarı': 'sec-fw', 'Yüklü programlar': 'sec-prog', 'Şüpheli bağlantılar': 'sec-conn', 'İmzasız / bilinmeyen işlemler': 'sec-proc', 'Başlangıç programları': 'sec-startup', 'Diskler': 'sec-disks', 'Temizlik': 'sec-clean' };
  function tagSecs(P) { Array.prototype.forEach.call(P.querySelectorAll('.sec'), function (s) { var h = s.querySelector('.sech'); if (!h) return; var t = h.firstChild ? String(h.firstChild.textContent || h.textContent).replace(/\s+$/, '') : ''; if (SEC_IDS[t]) s.id = SEC_IDS[t]; }); }
  // notif-fix: "Bak" / "Tümü" scrolls the detail list to the matching section (smooth) and flashes it
  function scrollToSec(id) {
    setTimeout(function () {
      var el = $(id), sc = $('detbody'); if (!el || !sc) return;
      var top = el.getBoundingClientRect().top - sc.getBoundingClientRect().top + sc.scrollTop - 4;
      // timer-driven smooth scroll (does not depend on animation frames, which pause while the window is behind a game)
      var from = sc.scrollTop, to = Math.max(0, Math.min(top, sc.scrollHeight - sc.clientHeight)), t0 = Date.now(), D = 320;
      var iv = setInterval(function () { var k = Math.min(1, (Date.now() - t0) / D), ez = 1 - Math.pow(1 - k, 3); sc.scrollTop = from + (to - from) * ez; if (k >= 1) clearInterval(iv); }, 16);
      el.classList.remove('sec-hl'); void el.offsetWidth; el.classList.add('sec-hl');
      setTimeout(function () { el.classList.remove('sec-hl'); }, 1000);
    }, 60);
  }
  function setDetail(d, sectionId) { detail = d; layout(); $('detbody').scrollTop = 0; if (d && sectionId) scrollToSec(sectionId); }
  $('dback-b').addEventListener('click', function () { setDetail(false); });
  function layout() {
    $('card').classList.toggle('mini', !cfg.expanded);
    $('collapsed').classList.toggle('hide', cfg.expanded); $('drawer').classList.toggle('hide', !cfg.expanded);
    if (!cfg.expanded) detail = false;
    $('g2').classList.toggle('hide', detail); $('det').classList.toggle('hide', !detail);
    $('det-title').textContent = cfg.tab === 'guv' ? 'Güvenlik · tüm ayrıntılar' : 'Depolama · tüm araçlar';
    $('chev').classList.toggle('up', cfg.expanded);
    $('tab-guv').classList.toggle('on', cfg.tab === 'guv'); $('tab-dep').classList.toggle('on', cfg.tab === 'dep');
    $('pane-guv').classList.toggle('hide', cfg.tab !== 'guv'); $('pane-dep').classList.toggle('hide', cfg.tab !== 'dep');
    render();
  }

  var downX = null, downY = null, downT = 0;
  $('collapsed').addEventListener('click', function (e) {
    if (e.target.closest('#pos-mini')) { togEdit(e); return; }
    if (editing) { if (e.target.closest('#chev-mini')) { togEdit(); $('chev').click(); } return; }   // posfix: a plain click does not open the card in edit mode; hotfix-1212: ">" ends edit mode and opens
    if (e.target.closest('#refresh-mini')) { e.stopPropagation(); $('refresh').click(); return; }
    if (e.target.closest('#chev-mini')) { e.stopPropagation(); $('chev').click(); return; }
    // plain click on the card (no drag) opens it
    if (downX !== null && Math.abs(e.screenX - downX) < 5 && Math.abs(e.screenY - downY) < 5 && Date.now() - downT < 700 && !e.target.closest('button')) {
      downX = null; if ($('modal').classList.contains('hide')) $('chev').click();
    }
  });
  $('collapsed').addEventListener('mousedown', function (e) {
    if (e.button !== 0) return;
    if (e.target.closest('#refresh-mini, #chev-mini, #pos-mini, button')) return;
    downX = e.screenX; downY = e.screenY; downT = Date.now();
    post('grab');
  });

  // ---------------- toast / modal
  var msgT;
  function toast(t, ms) { var m = $('msg'); m.textContent = t; m.classList.remove('hide'); clearTimeout(msgT); msgT = setTimeout(function () { m.classList.add('hide'); reportH(); }, ms || 6000); reportH(); }
  var modalCb = null;
  function confirmBox(title, text, yes, cb, danger, input) {
    $('mtitle').textContent = title; $('mtext').textContent = text; $('myes').textContent = yes || 'Onayla';
    $('myes').className = 'pb ' + (danger ? 'danger' : 'acc');
    $('minput').innerHTML = input ? input : '';
    modalCb = cb; $('modal').classList.remove('hide');
    if (!cfg.expanded) { post('h:420'); }
    var inp = $('minput').querySelector('input'); if (inp) { post('focus:1'); setTimeout(function () { inp.focus(); }, 80); }
  }
  function closeModal() { $('modal').classList.add('hide'); modalCb = null; post('focus:0'); lastH = 0; reportH(); }
  $('mno').addEventListener('click', closeModal);
  $('myes').addEventListener('click', function () {
    var cb = modalCb, vals = {}; Array.prototype.forEach.call($('minput').querySelectorAll('input'), function (i) { vals[i.name] = i.type === 'checkbox' ? i.checked : i.value; });
    if (cb && cb(vals) === false) return; closeModal();
  });
  document.addEventListener('keydown', function (e) { if (e.key === 'Escape' && !$('modal').classList.contains('hide')) closeModal(); if (e.key === 'Enter' && !$('modal').classList.contains('hide')) $('myes').click(); });

  // ---------------- collapsed card
  function scoreColor(s) { return s >= 80 ? '#3fd27a' : s >= 60 ? '#f0a030' : '#ff5b4a'; }
  function ring(score, size, sw) {
    sw = sw || 6;
    var r = size / 2 - sw - 1, c = 2 * Math.PI * r, d = c * Math.max(0, Math.min(100, score)) / 100, col = scoreColor(score);
    var fs = size > 66 ? 22 : size > 50 ? 18 : 13;
    return '<div class="ring" style="width:' + size + 'px;height:' + size + 'px"><svg viewBox="0 0 ' + size + ' ' + size + '"><circle cx="' + size / 2 + '" cy="' + size / 2 + '" r="' + r + '" stroke="rgba(255,255,255,.1)" stroke-width="' + sw + '"/>' +
      '<circle cx="' + size / 2 + '" cy="' + size / 2 + '" r="' + r + '" stroke="' + col + '" stroke-width="' + sw + '" stroke-dasharray="' + d.toFixed(1) + ' ' + c.toFixed(1) + '" transform="rotate(-90 ' + size / 2 + ' ' + size / 2 + ')" stroke-linecap="round"/></svg>' +
      '<div class="num" style="font-size:' + fs + 'px;color:' + col + '">' + (score == null ? '–' : score) + '</div></div>';
  }
  function defOn() { return sec && sec.def && sec.def.rt === true; }
  function fwOn() { return sec && sec.fw && sec.fw.length && sec.fw.every(function (f) { return f.on; }); }
  function barCls(p) { return p >= 90 ? 'hi' : p >= 75 ? 'mid' : 'ok'; }
  function renderCollapsed() {
    var s = sec ? sec.score : null, n = sec ? sec.ded.length : 0;
    var defL = sec ? (defOn() ? 'Açık' : 'Kapalı') : '…', fwL = sec ? (fwOn() ? 'Açık' : 'Kapalı') : '…';
    var defD = sec ? (defOn() ? 'ok' : 'bad') : '', fwD = sec ? (fwOn() ? 'ok' : 'bad') : '';
    var h = '<div class="slim">' + ring(s, 42, 4) +
      '<div class="mid"><div class="name">' +
        '<svg class="ico" viewBox="0 0 24 24"><path d="M12 3l8 3.2v5.8c0 5-3.4 8.6-8 9.8-4.6-1.2-8-4.8-8-9.8V6.2L12 3z"/><path d="M9 12.2l2.1 2.1L15.4 10"/></svg>' +
        '<span class="nt">Güvenlik ve Depolama</span>' +
      '</div>' + (n ? '<span class="badge sbadge">' + n + '</span>' : '') + '<div class="checks">' +
        '<span class="ck"><span class="dot ' + defD + '"></span>Defender <b>' + defL + '</b></span>' +
        '<span class="ck"><span class="dot ' + fwD + '"></span>Güv. duvarı <b>' + fwL + '</b></span>' +
      '</div></div>' +
      '<span class="gear sref" id="pos-mini" title="Konumu düzenle"><svg width="13" height="13" viewBox="0 0 24 24"><circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 1 1-4 0v-.09A1.65 1.65 0 0 0 9 19.4a1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 1 1 0-4h.09A1.65 1.65 0 0 0 4.6 9a1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06a1.65 1.65 0 0 0 1.82.33H9a1.65 1.65 0 0 0 1-1.51V3a2 2 0 1 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82V9a1.65 1.65 0 0 0 1.51 1H21a2 2 0 1 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1z"/></svg></span>' +
      '<span class="gear sref" id="refresh-mini" title="Yenile"><svg width="13" height="13" viewBox="0 0 24 24"><path d="M20 11a8 8 0 1 0-2.3 5.7M20 4v7h-7"/></svg></span>' +
      '<div class="chev schev" id="chev-mini" title="Daha fazla"><svg viewBox="0 0 24 24"><path d="M9 6l6 6-6 6"/></svg></div>' +
      '</div>';
    $('collapsed').innerHTML = h;
    var badge = $('badge'); badge.textContent = n; badge.classList.toggle('hide', !n);
  }

  // ---------------- Güvenlik tab
  function sw(on, attrs) { return '<span class="sw' + (on ? ' on' : '') + '" ' + attrs + '><i></i></span>'; }
  function ini(n) { return esc(String(n || '?').replace(/[^A-Za-z0-9ÇĞİÖŞÜçğıöşü]/g, '').substr(0, 2) || '?'); }
  function renderGuv() {
    if (!sec) { $('pane-guv').innerHTML = '<div class="sub">Denetleniyor…</div>'; return; }
    var d = sec.def || {}, L = '', R = '';
    // score
    L += '<div class="sec"><div class="sech">Güvenlik puanı</div><div class="box scorewrap">' + ring(sec.score, 64) + '<div class="ded">' +
      (sec.ded.length ? sec.ded.slice(0, 6).map(function (x) { return '<div><span>' + esc(x.t) + '</span><i>−' + x.p + '</i></div>'; }).join('') : '<div class="okl">Puanı düşüren bir şey yok</div>') + '</div></div></div>';
    // defender
    var defTxt = d.ok === false ? '<b class="warnc">Okunamadı</b>' : '<b class="' + (d.rt ? 'good' : 'badc') + '">' + (d.rt ? 'Gerçek zamanlı koruma açık' : 'Gerçek zamanlı koruma KAPALI') + '</b>';
    L += '<div class="sec"><div class="sech">Windows Defender</div><div class="box">' +
      '<div class="kv"><span>Durum</span>' + defTxt + '</div>' +
      '<div class="kv"><span>Virüs tanımları</span><b>' + esc(d.sigDate || '–') + (d.sigAge > 3 ? ' <span class="warnc">(' + d.sigAge + ' gün)</span>' : '') + '</b></div>' +
      '<div class="kv"><span>Son hızlı tarama</span><b>' + esc(d.scanAge > 1000 ? 'hiç' : (d.scanDate || '–')) + '</b></div>' +
      '<div class="kv"><span>Son 30 gün tehdit</span><b class="' + (d.threats > 0 ? 'badc' : 'good') + '">' + (d.threats < 0 ? '–' : d.threats ? d.threats + ' tehdit' : 'Yok') + '</b></div>' +
      '<button class="pb acc wide" id="b-scan"' + (d.scanning ? ' disabled' : '') + '>' + (d.scanning ? 'Taranıyor… (birkaç dakika)' : 'Hızlı tarama') + '</button></div></div>';
    // firewall
    L += '<div class="sec"><div class="sech">Güvenlik duvarı</div><div class="box">' + (sec.fw || []).map(function (f) {
      return '<div class="kv"><span>' + esc(f.n) + ' ağ</span>' + (f.on ? '<b class="good">Açık</b>' : '<span class="row"><b class="badc">Kapalı</b><button class="mini lim" data-fw="' + f.id + '">Aç</button></span>') + '</div>';
    }).join('') + '</div></div>';
    // windows update
    var wu = sec.wu || {}, wl = wu.list || [];
    L += '<div class="sec"><div class="sech">Windows güncellemesi <span class="sub">' + (wu.busy ? 'denetleniyor…' : wu.checked ? 'denetlendi ' + esc(wu.checked) : '') + '</span></div><div class="box">' +
      (wl.length ? wl.slice(0, 4).map(function (u) { return '<div class="item"><div class="nm"><div class="t" title="' + esc(u.t) + '">' + esc(u.t) + '</div></div><span class="sub">' + gb(u.size) + '</span></div>'; }).join('') +
        '<button class="pb acc wide" id="b-wu"' + (wu.installing ? ' disabled' : '') + '>' + (wu.installing ? 'Kuruluyor…' : wl.length + ' güncellemeyi yükle') + '</button>'
        : '<div class="kv"><span>' + (wu.err ? 'Denetlenemedi' : wu.checked ? 'Sistem güncel' : 'Henüz denetlenmedi') + '</span><button class="mini" id="b-wucheck"' + (wu.busy ? ' disabled' : '') + '>Denetle</button></div>') + '</div></div>';
    // eksik sürücüler (Sürücü güncelleme bölümünün üstünde, aynı stil)
    var ms = sec.miss || {}, ml2 = ms.list || [];
    var missBody;
    if (ms.busy) missBody = '<div class="kv"><span>Taranıyor…</span></div><div class="missbar"><i></i></div>';
    else if (!ms.done) missBody = '<div class="kv sub"><span>Taramak için Tara\'ya bas</span></div>';
    else if (ms.err) missBody = '<div class="kv"><span>Tarama yapılamadı</span></div>';
    else if (!ml2.length) missBody = '<div class="row sub"><span class="dot tq"></span> Tüm sürücüler yüklü</div>';
    else missBody = ml2.map(function (d, i) {
      var right = d.uid ? '<button class="mini" data-drvins="' + i + '">Yükle</button>' : '<span class="sub">Uyumlu sürücü bulunamadı</span>';
      return '<div class="item"><span class="dot" style="background:#FF7E73"></span><div class="nm"><div class="t" title="' + esc(d.name) + '">' + esc(d.name) + '</div><div class="sub">' + esc(d.status) + (d.uid ? ' · <span style="opacity:.6">Windows Update</span>' : '') + '</div></div>' + right + '</div>';
    }).join('');
    L += '<div class="sec" id="sec-miss"><div class="sech">Eksik sürücüler<button class="mini" id="b-drvscan"' + (ms.busy ? ' disabled' : '') + ' style="margin-left:6px">Tara</button></div><div class="box">' + missBody + '</div></div>';
    // drivers
    var dl = sec.drv || [];
    L += '<div class="sec"><div class="sech">Sürücü güncelleme</div><div class="box">' +
      (dl.length ? dl.slice(0, 3).map(function (u) { return '<div class="item"><div class="nm"><div class="t" title="' + esc(u.t) + '">' + esc(u.t) + '</div></div></div>'; }).join('') + '<button class="pb wide" id="b-drv"' + (wu.installing ? ' disabled' : '') + '>Sürücüleri güncelle</button>'
        : '<div class="kv"><span>' + (wu.checked ? 'Windows Update\'te yeni sürücü yok' : 'Denetleniyor…') + '</span></div>') + '</div></div>';

    // startup
    var st = sec.startup || [];
    R += '<div class="sec"><div class="sech">Başlangıç programları <span class="sub">' + st.filter(function (s) { return s.on; }).length + ' / ' + st.length + ' açık</span></div><div class="box list">' +
      (st.length ? st.map(function (s, i) {
        return '<div class="item"><span class="appico">' + ini(s.name) + '</span><div class="nm"><div class="t" title="' + esc(s.cmd) + '">' + esc(s.name) + '</div><div class="sub">' + esc([s.pub, s.impact].filter(Boolean).join(' · ') || base(s.exe)) + (s.admin ? ' · tüm kullanıcılar' : '') + '</div></div>' + sw(s.on, 'data-st="' + i + '"') + '</div>';
      }).join('') : '<div class="sub">Başlangıç programı yok</div>') + '</div></div>';
    // suspicious connections
    var cs = sec.conns || [];
    R += '<div class="sec"><div class="sech">Şüpheli bağlantılar <span class="sub">' + sec.connTotal + ' açık bağlantı tarandı</span></div><div class="box list">' +
      (cs.length ? cs.map(function (c, i) {
        var hint = appHint(c);
        return '<div class="item"><span class="appico" style="color:#ffb0a6">' + ini(c.name) + '</span><div class="nm"><div class="t" title="' + esc(c.path) + '">' + esc(c.name) + ' → ' + esc(c.ip) + ':' + c.port + (c.cc ? '<span class="flag">' + esc(c.cc) + '</span>' : '') + '</div><div class="sub" title="' + esc(c.org || hint || '') + '">' + esc([c.country, c.reason].filter(Boolean).join(' · ')) + (hint ? '<br>' + esc(hint) : '') + '</div></div>' +
          (c.blocked ? '<button class="mini lim" data-unblock="' + i + '">Engeli kaldır</button>' : (c.prot ? '<button class="mini" disabled title="' + esc(NOTE_PROT) + '">Engelle</button>' : '<button class="mini danger" data-block="' + i + '">Engelle</button>')) + '</div>';
      }).join('') : '<div class="row sub"><span class="dot ok"></span> Şüpheli bağlantı yok</div>') + '</div></div>';
    // unsigned processes
    var ps = sec.procs || [];
    R += '<div class="sec"><div class="sech">İmzasız / bilinmeyen işlemler <span class="sub">' + ps.length + '</span></div><div class="box list">' +
      (ps.length ? ps.map(function (p, i) {
        var phint = appHint(p);
        return '<div class="item"><span class="appico">' + ini(p.name) + '</span><div class="nm"><div class="t" title="' + esc(p.path) + '">' + esc(p.name) + (p.count > 1 ? ' <span class="sub">×' + p.count + '</span>' : '') + '</div><div class="sub" title="' + esc(p.path) + '">' + esc((p.risky ? 'riskli konum · ' : '') + (p.net ? 'internete bağlı · ' : '') + (p.pub || p.path)) + (phint ? '<br>' + esc(phint) : '') + '</div></div>' +
          '<button class="mini" data-trust="' + i + '" title="Tanıyorum, listede gösterme">Tanıyorum</button>' + (p.prot ? '<button class="mini" disabled title="' + esc(NOTE_PROT) + '">Kapat</button>' : '<button class="mini danger" data-kill="' + i + '">Kapat</button>') + '</div>';
      }).join('') : '<div class="row sub"><span class="dot ok"></span> İmzasız işlem yok</div>') + '</div></div>';
    // maintenance
    var ml = null; try { ml = sec.maintLast ? JSON.parse(sec.maintLast) : null; } catch (e) { }
    R += '<div class="sec"><div class="box"><div class="kv"><span>Haftalık otomatik bakım</span>' + sw(sec.maint, 'id="sw-maint"') + '</div>' +
      '<div class="note">Her pazar 12:00: hızlı Defender taraması ve 2 saatten eski geçici dosyaların temizliği. Başka bir şey silinmez.' + (ml ? '<br>Son bakım: ' + esc(ml.at) + ' · ' + esc(ml.scan) + ' · ' + gb(ml.freed) + ' temizlendi' : '') + '</div></div></div>';
    $('pane-guv').innerHTML = '<div>' + L + '</div><div>' + R + '</div>'; tagSecs($('pane-guv'));
    var P = $('pane-guv');
    on(P, '#b-scan', function () { act('mpscan'); toast('Hızlı tarama başladı'); });
    on(P, '#b-wucheck', function () { act('wucheck'); });
    on(P, '#b-drvscan', function () { act('drvscan'); });
    each(P, '[data-drvins]', function (el) { el.onclick = function () { var d = ml2[+el.getAttribute('data-drvins')]; if (!d || !d.uid) return; confirmBox('Sürücü yükle', d.name + ' için Windows Update sürücüsü indirilip kurulacak. Windows yönetici izni isteyebilir.', 'Yükle', function () { act('drvinstall', { id: d.uid }); toast('Sürücü kuruluyor…', 9000); }); }; });
    on(P, '#b-wu', function () { confirmBox('Windows güncellemeleri', wl.length + ' güncelleme indirilip kurulacak. İlk seferde Windows yönetici izni isteyebilir; bazı güncellemeler yeniden başlatma gerektirebilir.', 'Yükle', function () { act('wuinstall', { kind: 'software' }); toast('Güncellemeler kuruluyor, bitince haber vereceğim', 9000); }); });
    on(P, '#b-drv', function () { confirmBox('Sürücü güncelleme', dl.length + ' sürücü Windows Update üzerinden kurulacak.', 'Güncelle', function () { act('wuinstall', { kind: 'driver' }); toast('Sürücüler kuruluyor…', 9000); }); });
    each(P, '[data-fw]', function (el) { el.onclick = function () { act('fwon', { p: el.getAttribute('data-fw') }); }; });
    each(P, '[data-st]', function (el) { el.onclick = function () { var s = st[+el.getAttribute('data-st')]; el.classList.toggle('on'); act('startup', { id: s.id, on: !s.on }); }; });
    each(P, '[data-block]', function (el) { el.onclick = function () { var c = cs[+el.getAttribute('data-block')]; var body = c.name + ' programının internete erişimi güvenlik duvarıyla engellenecek.\n' + c.path + '\n\nAynı engel Ağ widget\'ındaki listede de görünür; oradan ya da buradan kaldırabilirsin.'; if (isEdgeApp(c)) body += '\n\n' + NOTE_EDGE; confirmBox('İnternet erişimini engelle', body, 'Engelle', function () { act('block', { path: c.path }); toast('Engelleniyor…'); }, true); }; });
    each(P, '[data-unblock]', function (el) { el.onclick = function () { var c = cs[+el.getAttribute('data-unblock')]; act('unblock', { path: c.path }); toast('Engel kaldırılıyor…'); }; });
    each(P, '[data-kill]', function (el) { el.onclick = function () { var p = ps[+el.getAttribute('data-kill')]; confirmBox('İşlemi kapat', p.name + ' kapatılacak (' + p.count + ' işlem). Kaydedilmemiş verisi varsa kaybolabilir.\n' + p.path, 'Kapat', function () { act('kill', { path: p.path }); }, true); }; });
    each(P, '[data-trust]', function (el) { el.onclick = function () { var p = ps[+el.getAttribute('data-trust')]; act('trust', { path: p.path }); toast(p.name + ' artık listede gösterilmeyecek'); }; });
    on(P, '#sw-maint', function () { act('maint', { on: !sec.maint }); this.classList.toggle('on'); });
  }

  // ---------------- Depolama tab
  function renderDep() {
    if (!sto) { $('pane-dep').innerHTML = '<div class="sub">Yükleniyor…</div>'; return; }
    var L = '', R = '', sc = sto.scan || {};
    // disks
    L += '<div class="sec"><div class="sech">Diskler <button class="mini" id="b-smart" title="Sıcaklık, yıpranma ve çalışma saati (yönetici izni gerekir)">SMART ayrıntısı</button></div><div class="cols" style="flex-wrap:wrap">' + (sto.disks || []).map(function (d) {
      var p = d.phys || {}, hl = p.health === 0 ? '<b class="good">İyi</b>' : p.health === 1 ? '<b class="warnc">Uyarı</b>' : p.health === 2 ? '<b class="badc">Sorunlu</b>' : '<b>–</b>';
      var extra = [p.temp != null && p.temp > 0 ? p.temp + ' °C' : '', p.wear != null ? 'yıpranma %' + p.wear : '', p.hours ? Math.round(p.hours) + ' saat' : ''].filter(Boolean).join(' · ');
      return '<div class="box disk" style="flex:1;min-width:140px"><div class="top"><b>' + d.l + ':</b> <span class="sub">' + esc(d.removable ? 'USB' : [p.bus, p.media].filter(Boolean).join(' ') || d.label) + '</span></div><div class="gbar ' + barCls(d.pct) + '"><i style="width:' + d.pct + '%"></i></div>' +
        '<div class="sub" style="margin-top:3px">' + gb(d.total - d.free) + ' / ' + gb(d.total) + ' · ' + gb(d.free) + ' boş</div><div class="kv" style="margin-top:2px"><span>Sağlık</span>' + hl + '</div><div class="sub">' + esc(extra || p.name || '') + '</div></div>';
    }).join('') + '</div></div>';
    // folders
    var fo = sc.folders || [], mx = fo.length ? fo[0].size : 1;
    L += '<div class="sec"><div class="sech">En çok yer kaplayan klasörler <span class="sub">' + (sto.scanRunning ? 'taranıyor: ' + esc(sto.scanProgress) : sc.at ? 'tarandı ' + esc(sc.at) : '') + ' <button class="mini" id="b-rescan"' + (sto.scanRunning ? ' disabled' : '') + '>Tara</button></span></div><div class="box">' +
      (fo.length ? fo.slice(0, 6).map(function (f) { return '<div class="kv" style="cursor:pointer" data-open="' + esc(f.path) + '"><span title="' + esc(f.path) + '">' + esc(f.n) + '</span><b>' + gb(f.size) + '</b></div><div class="gbar acc" style="margin:0 0 4px"><i style="width:' + Math.max(2, f.size * 100 / mx) + '%"></i></div>'; }).join('')
        : '<div class="sub">' + (sto.scanRunning ? 'Arka planda taranıyor, birkaç dakika sürebilir…' : 'Henüz taranmadı') + '</div>') + '</div></div>';
    // large files
    var lg = sc.large || [];
    L += '<div class="sec"><div class="sech">Büyük ve gereksiz dosyalar</div><div class="box list">' +
      (lg.length ? lg.map(function (f, i) { return '<div class="item"><div class="nm"><div class="t" title="' + esc(f.path) + '" data-reveal="' + esc(f.path) + '" style="cursor:pointer">' + esc(base(f.path)) + '</div><div class="sub">' + gb(f.size) + (f.why ? ' · ' + esc(f.why) : '') + '</div></div><button class="mini danger" data-rec="L' + i + '">Çöp kutusuna</button></div>'; }).join('')
        : '<div class="sub">' + (sc.at ? '300 MB üstü dosya yok' : 'Tarama bekleniyor') + '</div>') + '</div></div>';
    // duplicates
    var du = sc.dups || [];
    L += '<div class="sec"><div class="sech">Yinelenen dosyalar <span class="sub">' + (du.length ? gb(du.reduce(function (a, d) { return a + d.waste; }, 0)) + ' boşa' : '') + '</span></div><div class="box list">' +
      (du.length ? du.map(function (d, i) {
        return '<div class="dup"><div class="h"><span>' + esc(base(d.files[0])) + '</span><span class="sub">' + d.files.length + ' kopya · ' + gb(d.size) + (d.sure ? '' : ' · büyük dosya, örnekleyerek karşılaştırıldı') + '</span></div>' +
          d.files.map(function (f, j) { return '<div class="item"><div class="nm"><div class="sub" title="' + esc(f) + '" data-reveal="' + esc(f) + '" style="cursor:pointer">' + esc(f) + '</div></div><button class="mini danger" data-rec="D' + i + '_' + j + '">Çöp kutusuna</button></div>'; }).join('') + '</div>';
      }).join('') : '<div class="sub">' + (sc.at ? 'Yinelenen dosya bulunmadı' : 'Tarama bekleniyor') + '</div>') + '</div></div>';
    // downloads organizer
    var dp = sto.dl;
    L += '<div class="sec"><div class="sech">İndirilenler\'i düzenle</div><div class="box">' +
      (dp ? (dp.total ? '<div class="sub">' + dp.cats.map(function (c) { return esc(c.n) + ' ' + c.c; }).join(' · ') + '</div><button class="pb acc wide" id="b-dlapply">' + dp.total + ' dosyayı klasörlere ayır</button>' : '<div class="sub">Düzenlenecek dosya yok</div>') : '<button class="pb wide" id="b-dlplan">Önizle</button>') +
      (sto.dlUndo ? '<button class="pb wide" id="b-dlundo">Son düzenlemeyi geri al</button>' : '') + '<div class="note">Dosyalar silinmez, Görseller / Belgeler / Kurulumlar gibi alt klasörlere taşınır. Son 10 dakikada inenlere dokunulmaz.</div></div></div>';

    // battery
    var b = sto.bat || {}, en = sto.energy || [];
    R += '<div class="sec"><div class="sech">Pil ve enerji <span class="sub">' + esc(b.at ? 'rapor ' + b.at : '') + '</span></div><div class="box">' +
      (b.has ? '<div class="kv"><span>Pil sağlığı</span><b class="' + (b.health >= 70 ? 'good' : b.health >= 45 ? 'warnc' : 'badc') + '">%' + b.health + '</b></div><div class="gbar ' + (b.health >= 70 ? 'ok' : b.health >= 45 ? 'mid' : 'hi') + '"><i style="width:' + Math.max(0, b.health) + '%"></i></div>' +
        '<div class="kv" style="margin-top:3px"><span>Kapasite</span><b>' + Math.round(b.full / 1000) + ' / ' + Math.round(b.design / 1000) + ' Wh</b></div><div class="kv"><span>Şarj döngüsü</span><b>' + (b.cycles >= 0 ? b.cycles : '–') + '</b></div>' : '<div class="sub">Pil bilgisi yok</div>') +
      (en.length ? '<div class="sub" style="margin-top:4px">En çok enerji kullananlar (tahmini, işlemci kullanımından)</div>' + en.map(function (e) { return '<div class="kv"><span>' + esc(e.n) + '</span><b>%' + e.pct + '</b></div>'; }).join('') : '') + '</div></div>';
    // cleanup
    var bin = sto.bin || {}, tu = sc.tempUser, ts = sc.tempSys;
    R += '<div class="sec"><div class="sech">Temizlik</div><div class="box">' +
      '<div class="kv"><span>Çöp kutusu · ' + (bin.count >= 0 ? bin.count + ' öğe' : '–') + '</span><span class="row"><b>' + gb(bin.size) + '</b><button class="mini danger" id="b-bin"' + (bin.count > 0 ? '' : ' disabled') + '>Boşalt</button></span></div>' +
      '<div class="kv"><span>Geçici ve gereksiz dosyalar</span><span class="row"><b>' + (tu != null ? gb(tu) + (ts ? ' + ' + gb(ts) : '') : '–') + '</b><button class="mini danger" id="b-temp">Temizle</button></span></div>' +
      '<div class="note">Geçici dosyalar, küçük resim önbelleği, Windows geçici ve güncelleme önbelleği, hata raporları. Kullanımdaki ve son 2 saatte oluşan dosyalara dokunulmaz.</div></div></div>';
    // browsers
    var br = sc.browsers || [];
    R += '<div class="sec"><div class="sech">Tarayıcı temizliği</div><div class="box">' +
      (br.length ? br.map(function (x) { return '<div class="kv"><span>' + esc(x.n) + '</span><b>' + gb(x.size) + '</b></div>'; }).join('') + '<button class="pb wide" id="b-browser">Önbelleği temizle</button>' : '<div class="sub">' + (sc.at ? 'Tarayıcı önbelleği bulunamadı' : 'Tarama bekleniyor') + '</div>') +
      '<div class="note">Sadece önbellek silinir; şifreler, çerezler ve oturumlar korunur. Tarayıcı açıksa atlanır.</div></div></div>';
    // vault
    var v = sto.vault || {};
    R += '<div class="sec"><div class="sech">Şifreli klasör</div><div class="box">' +
      (!v.exists ? '<div class="sub">Şifreyle korunan bir klasör oluştur. Dosyalar AES-256 ile şifrelenir.</div><button class="pb acc wide" id="b-vcreate">Şifreli klasör oluştur</button>'
        : '<div class="kv"><span>' + esc(base(v.path)) + '</span><b class="' + (v.open ? 'warnc' : 'good') + '">' + (v.open ? 'Açık' : 'Kilitli · ' + v.files + ' dosya') + '</b></div>' +
        (v.open ? '<div class="row" style="gap:6px;margin-top:5px"><button class="pb" style="flex:1" id="b-vshow">Klasörü göster</button><button class="pb acc" style="flex:1" id="b-vlock">Kilitle</button></div>' : '<button class="pb acc wide" id="b-vopen">Kilidi aç</button>')) +
      '<div class="note">Şifreyi unutursan dosyalar açılamaz. Kilitlerken her dosya şifrelenip doğrulandıktan sonra açık kopyası kaldırılır.</div></div></div>';
    // programs
    var ups = sto.upgrades || [];
    R += '<div class="sec"><div class="sech">Yüklü programlar <span class="sub">' + (sto.progs || []).length + (ups.length ? ' · ' + ups.length + ' güncelleme' : '') + (sto.wingetBusy ? ' · denetleniyor…' : '') + '</span></div><div class="box">' +
      '<div class="search"><svg viewBox="0 0 24 24"><circle cx="11" cy="11" r="6"/><path d="M20 20l-4.5-4.5"/></svg><input id="pq" placeholder="Program ara" value="' + esc(progQ) + '"></div><div class="list tall" id="plist"></div>' +
      ((sto.recent || []).length ? '<div class="note">Son 30 günde yüklenen: ' + sto.recent.map(esc).join(', ') + '</div>' : '') + '</div></div>';
    $('pane-dep').innerHTML = '<div>' + L + '</div><div>' + R + '</div>'; tagSecs($('pane-dep'));
    renderProgs();
    var P = $('pane-dep');
    on(P, '#b-smart', function () { act('smart'); toast('Disk sağlığı okunuyor (ilk seferde yönetici izni istenir)…'); });
    on(P, '#b-rescan', function () { act('rescan'); toast('Tarama arka planda başladı'); });
    each(P, '[data-open]', function (el) { el.onclick = function () { act('open', { path: el.getAttribute('data-open') }); }; });
    each(P, '[data-reveal]', function (el) { el.onclick = function () { act('reveal', { path: el.getAttribute('data-reveal') }); }; });
    each(P, '[data-rec]', function (el) {
      el.onclick = function () {
        var k = el.getAttribute('data-rec'), path, size;
        if (k[0] === 'L') { var f = lg[+k.substr(1)]; path = f.path; size = f.size; } else { var ij = k.substr(1).split('_'), d = du[+ij[0]]; path = d.files[+ij[1]]; size = d.size; }
        confirmBox('Çöp kutusuna gönder', base(path) + ' (' + gb(size) + ') çöp kutusuna gönderilecek. Gerekirse çöp kutusundan geri alabilirsin.\n' + path, 'Gönder', function () { act('recycle', { path: path }); }, true);
      };
    });
    on(P, '#b-dlplan', function () { act('dlplan'); });
    on(P, '#b-dlapply', function () { confirmBox('İndirilenler\'i düzenle', dp.total + ' dosya türüne göre alt klasörlere taşınacak (' + dp.cats.map(function (c) { return c.n + ' ' + c.c; }).join(', ') + '). Hiçbir dosya silinmez, geri alınabilir.', 'Düzenle', function () { act('dlapply'); }); });
    on(P, '#b-dlundo', function () { act('dlundo'); });
    on(P, '#b-bin', function () { confirmBox('Çöp kutusunu boşalt', 'Çöp kutusundaki ' + bin.count + ' öğe (' + gb(bin.size) + ') KALICI olarak silinecek. Bu geri alınamaz.', 'Kalıcı sil', function () { act('binempty'); }, true); });
    on(P, '#b-temp', function () { confirmBox('Geçici dosyaları temizle', 'Geçici dosyalar, küçük resim önbelleği, Windows geçici ve güncelleme önbelleği ile hata raporları silinecek. Bunlar Windows ve programların yeniden oluşturduğu dosyalardır; kişisel dosyalarına dokunulmaz. Windows kısmı için ilk seferde yönetici izni istenir.', 'Temizle', function () { act('tempclean'); toast('Temizleniyor…', 20000); }, true); });
    on(P, '#b-browser', function () {
      confirmBox('Tarayıcı önbelleğini temizle', 'Seçtiğin tarayıcıların önbelleği silinecek (şifreler, çerezler ve oturumlar kalır). Açık olan tarayıcı atlanır; önce kapat.', 'Temizle', function (v) {
        var names = br.map(function (x) { return x.n; }).filter(function (n) { return v['b_' + n]; }); act('browserclean', { names: names.join(',') });
      }, true, br.map(function (x) { return '<label class="chk"><input type="checkbox" name="b_' + esc(x.n) + '" checked> ' + esc(x.n) + ' · ' + gb(x.size) + '</label>'; }).join(''));
    });
    on(P, '#b-vcreate', function () {
      confirmBox('Şifreli klasör oluştur', 'Klasör: ' + v.path + '\nŞifreyi unutursan dosyalar kurtarılamaz.', 'Oluştur', function (x) {
        if ((x.pw || '').length < 6) { toast('Şifre en az 6 karakter olmalı'); return false; } if (x.pw !== x.pw2) { toast('Şifreler aynı değil'); return false; } act('vaultcreate', { pw: x.pw });
      }, false, '<input type="password" name="pw" placeholder="Şifre (en az 6 karakter)"><input type="password" name="pw2" placeholder="Şifre tekrar">');
    });
    on(P, '#b-vopen', function () { confirmBox('Kilidi aç', 'Dosyalar “Açık” klasörüne çözülecek.', 'Aç', function (x) { act('vaultopen', { pw: x.pw }); toast('Açılıyor…'); }, false, '<input type="password" name="pw" placeholder="Şifre">'); });
    on(P, '#b-vlock', function () { confirmBox('Kilitle', 'Açık klasördeki her dosya şifrelenip doğrulanacak, sonra açık kopyalar kaldırılacak. Dosyaları kullanan programları kapat.', 'Kilitle', function (x) { act('vaultlock', { pw: x.pw }); toast('Kilitleniyor…', 20000); }, false, '<input type="password" name="pw" placeholder="Şifre">'); });
    on(P, '#b-vshow', function () { act('vaultshow'); });
    var pq = $('pq');
    pq.addEventListener('focus', function () { post('focus:1'); });
    pq.addEventListener('blur', function () { if ($('modal').classList.contains('hide')) post('focus:0'); });
    pq.addEventListener('input', function () { progQ = pq.value; renderProgs(); });
  }
  function renderProgs() {
    var el = $('plist'); if (!el || !sto) return;
    var ups = {}; (sto.upgrades || []).forEach(function (u) { ups[u.n.toLowerCase()] = u; });
    function upFor(n) { var l = n.toLowerCase(); if (ups[l]) return ups[l]; for (var k in ups) { if (k.length > 3 && (l.indexOf(k) === 0 || k.indexOf(l) === 0)) return ups[k]; } return null; }
    var q = progQ.trim().toLowerCase(), list = (sto.progs || []).filter(function (p) { return !q || p.n.toLowerCase().indexOf(q) >= 0 || String(p.pub).toLowerCase().indexOf(q) >= 0; });
    list.sort(function (a, b) { return (upFor(b.n) ? 1 : 0) - (upFor(a.n) ? 1 : 0); });
    el.innerHTML = list.slice(0, 120).map(function (p, i) {
      var u = upFor(p.n);
      return '<div class="item"><span class="appico">' + ini(p.n) + '</span><div class="nm"><div class="t" title="' + esc(p.n) + '">' + esc(p.n) + '</div><div class="sub">' + esc([p.v, u ? '→ ' + u.av : '', p.size > 0 ? gb(p.size) : '', p.date].filter(Boolean).join(' · ')) + '</div></div>' +
        (u ? '<button class="mini lim" data-up="' + esc(u.id) + '" data-n="' + esc(p.n) + '">Güncelle</button>' : '') + '<button class="mini danger" data-un="' + i + '">Kaldır</button></div>';
    }).join('') || '<div class="sub">Program bulunamadı</div>';
    each(el, '[data-up]', function (b) { b.onclick = function () { var id = b.getAttribute('data-up'), n = b.getAttribute('data-n'); confirmBox('Programı güncelle', n + ' winget ile güncellenecek (' + id + '). Kurulum yönetici izni isteyebilir.', 'Güncelle', function () { act('upgrade', { id: id }); }); }; });
    each(el, '[data-un]', function (b) { b.onclick = function () { var p = list[+b.getAttribute('data-un')]; confirmBox('Programı kaldır', p.n + ' kaldırılacak. Programın kendi kaldırma penceresi açılır; orada da onaylaman gerekir.', 'Kaldır', function () { act('uninstall', { key: p.key }); }, true); }; });
  }

  // ---------------- gs2 compact open layout (376×430 window, one tab at a time)
  var G2I = {
    shield: '<path d="M12 3l7 3v5c0 4.5-3 8.3-7 10-4-1.7-7-5.5-7-10V6z"/><path d="M9 12l2 2 4-4"/>',
    refresh: '<path d="M20 11a8 8 0 1 0-2.3 5.7"/><path d="M20 5v6h-6"/>',
    block: '<circle cx="12" cy="12" r="9"/><path d="M5.6 5.6l12.8 12.8"/>',
    search: '<circle cx="11" cy="11" r="7"/><path d="M20 20l-4-4"/>',
    disk: '<rect x="3" y="5" width="18" height="14" rx="3"/><path d="M7 15h.01M11 15h6"/>',
    broom: '<path d="M14 4l6 6M12 8l4 4-5 8-7-7z"/><path d="M7 13l4 4"/>'
  };
  var G2C = { mint: 'var(--d-mint)', amber: 'var(--d-amber)', coral: 'var(--d-coral)', blue: 'var(--d-blue)', t2: 'rgba(235,245,255,.74)' };
  function g2ic(n, s) { return '<svg class="g2i" viewBox="0 0 24 24" style="width:' + s + 'px;height:' + s + 'px">' + G2I[n] + '</svg>'; }
  function g2ring(score, size, sw) {
    var r = (size - sw) / 2, c = 2 * Math.PI * r, d = c * Math.max(0, Math.min(100, score || 0)) / 100;
    var col = score == null ? 'rgba(255,255,255,.2)' : score >= 80 ? G2C.mint : score >= 60 ? G2C.amber : G2C.coral;
    return '<svg width="' + size + '" height="' + size + '" viewBox="0 0 ' + size + ' ' + size + '" style="transform:rotate(-90deg);display:block"><circle cx="' + size / 2 + '" cy="' + size / 2 + '" r="' + r + '" stroke="rgba(255,255,255,.09)" stroke-width="' + sw + '"/>' +
      '<circle cx="' + size / 2 + '" cy="' + size / 2 + '" r="' + r + '" stroke="' + col + '" stroke-width="' + sw + '" stroke-dasharray="' + d.toFixed(1) + ' ' + c.toFixed(1) + '" stroke-linecap="round"/></svg>';
  }
  function daysAgo(n) { return n <= 0 ? 'bugün' : n === 1 ? 'dün' : n + ' gün önce'; }
  // warnings with an action, built from the same data the detail view uses
  function g2Alerts() {
    var a = [], d = sec.def || {}, fw = sec.fw || [], fwOff = fw.filter(function (f) { return !f.on; });
    if (d.ok !== false && d.rt === false) a.push({ t: 'Gerçek zamanlı koruma kapalı', s: 'Windows Defender', col: G2C.coral, det: 1 });
    if (fwOff.length) a.push({ t: fwOff.length === 1 ? esc(fwOff[0].n) + ' ağ profili kapalı' : fwOff.length + ' güvenlik duvarı profili kapalı', s: 'Güvenlik duvarı', col: G2C.coral,
      btn: fwOff.length === 1 ? 'Aç' : 'Tümü', fw: fwOff.length === 1 ? fwOff[0].id : null });
    if (d.threats > 0) a.push({ t: 'Son 30 günde ' + d.threats + ' tehdit bulundu', s: 'Windows Defender', col: G2C.coral, det: 1 });
    if (d.scanAge > 14) a.push({ t: 'Hızlı tarama gecikti', s: 'Son tarama ' + (d.scanAge > 1000 ? 'hiç yapılmadı' : daysAgo(d.scanAge)), col: G2C.amber, btn: d.scanning ? null : 'Tara', scan: 1 });
    if (d.sigAge > 3) a.push({ t: 'Virüs tanımları eski', s: d.sigAge + ' gündür güncellenmedi', col: G2C.amber, det: 1, secId: 'sec-def' });
    var cs = (sec.conns || []).filter(function (c) { return !c.blocked; });
    if (cs.length) a.push({ t: cs.length + ' şüpheli bağlantı', s: 'Ağ bağlantıları', col: G2C.coral, det: 1, secId: 'sec-conn' });
    var ps = sec.procs || [];
    if (ps.length) a.push({ t: ps.length + ' imzasız / bilinmeyen işlem', s: 'Çalışan işlemler', col: G2C.amber, det: 1, secId: 'sec-proc' });
    var wl = (sec.wu || {}).list || [];
    if (wl.length) a.push({ t: wl.length + ' Windows güncellemesi bekliyor', s: 'Windows güncellemesi', col: G2C.amber, det: 1, secId: 'sec-wu' });
    // anything else that lowers the score and isn't covered above
    (sec.ded || []).forEach(function (x) {
      var t = String(x.t || '');
      if (/güvenlik duvarı|gerçek zamanlı|tanım|tarama|tehdit|şüpheli|imzasız|Windows güncelleme/i.test(t)) return;
      a.push({ t: esc(t), s: 'Puan −' + x.p, col: G2C.amber, det: 1 });
    });
    return a;
  }
  function g2Chip(icn, t, v, col) {
    return '<div class="chipst"><span class="cico" style="background:color-mix(in srgb,' + col + ' 13%,transparent);color:' + col + '">' + g2ic(icn, 15) + '</span><div class="ct"><b>' + t + '</b><span style="color:' + col + '">' + v + '</span></div></div>';
  }
  function renderG2Guv() {
    var G = $('g2');
    if (!sec) { G.innerHTML = '<div class="sub" style="padding:8px 2px">Denetleniyor…</div>'; return; }
    var d = sec.def || {}, fw = sec.fw || [], fwOnN = fw.filter(function (f) { return f.on; }).length;
    var n = (sec.ded || []).length, sc = sec.score;
    var word = sc >= 60 ? 'İyi' : sc >= 40 ? 'Orta' : 'Zayıf';
    var head = sc == null ? '…' : word + (n ? ', ' + n + ' sorun var' : ', sorun yok');
    var ded = sec.ded || [];
    var sub = n ? esc(ded[0].t) + (n > 1 ? ' <span class="g2more">+' + (n - 1) + '</span>' : '') : 'Puanı düşüren bir şey yok';
    var h = '<div class="g2score">' +
      '<div class="g2ring">' + g2ring(sc, 58, 6) + '<div class="v num">' + (sc == null ? '–' : sc) + '</div></div>' +
      '<div class="g2st"><div class="h">' + head + '</div><div class="s">' + sub + '</div></div>' +
      (n ? '<span class="g2btn pri" id="g2-fix">Düzelt</span>' : '') + '</div>';
    var rtV = d.ok === false ? 'Okunamadı' : d.rt ? 'Açık' : 'Kapalı', rtC = d.ok === false ? G2C.t2 : d.rt ? G2C.mint : G2C.coral;
    var sgV = d.sigAge == null ? '–' : d.sigAge > 3 ? d.sigAge + ' gün eski' : 'Güncel', sgC = d.sigAge == null ? G2C.t2 : d.sigAge > 3 ? G2C.amber : G2C.mint;
    var fwV = fw.length ? fwOnN + '/' + fw.length + ' açık' : '–', fwC = !fw.length ? G2C.t2 : fwOnN === fw.length ? G2C.mint : G2C.coral;
    var scV = d.scanAge == null ? '–' : d.scanAge > 1000 ? 'hiç' : daysAgo(d.scanAge), scC = d.scanAge == null ? G2C.t2 : d.scanAge > 14 ? G2C.amber : G2C.mint;
    if (d.scanning) { scV = 'taranıyor…'; scC = G2C.blue; }
    h += '<div class="g2grid">' + g2Chip('shield', 'Gerçek zamanlı', rtV, rtC) + g2Chip('refresh', 'Tanımlar', sgV, sgC) + g2Chip('block', 'Güvenlik duvarı', fwV, fwC) + g2Chip('search', 'Son tarama', scV, scC) + '</div>';
    var al = g2Alerts();
    h += '<div class="g2sh"><span>Uyarılar</span><span class="sp"></span><span class="g2all" id="g2-all">Tümü ›</span></div>';
    h += '<div class="g2list">' + (al.length ? al.slice(0, 2).map(function (x, i) {
      return '<div class="g2ar' + (i ? ' bt' : '') + '"><span class="dot" style="background:' + x.col + '"></span><div class="tx"><div class="t">' + x.t + '</div><div class="s">' + x.s + '</div></div>' +
        (x.btn ? '<span class="g2btn sm" data-al="' + i + '">' + x.btn + '</span>' : x.det ? '<span class="g2btn sm" data-al="' + i + '">Bak</span>' : '') + '</div>';
    }).join('') : '<div class="g2ar"><span class="dot ok"></span><div class="tx"><div class="t">Uyarı yok</div><div class="s">Her şey yolunda görünüyor</div></div></div>') + '</div>';
    G.innerHTML = h;
    on(G, '#g2-fix', function () { var f = al[0]; setDetail(true, f && f.secId); });
    on(G, '#g2-all', function () { setDetail(true); });
    each(G, '[data-al]', function (el) {
      el.onclick = function () {
        var x = al[+el.getAttribute('data-al')];
        if (x.fw != null) { act('fwon', { p: x.fw }); toast('Güvenlik duvarı açılıyor…'); }
        else if (x.scan) { act('mpscan'); toast('Hızlı tarama başladı'); }
        else setDetail(true, x.secId);
      };
    });
  }
  function renderG2Dep() {
    var G = $('g2');
    if (!sto) { G.innerHTML = '<div class="sub" style="padding:8px 2px">Yükleniyor…</div>'; return; }
    var disks = (sto.disks || []).filter(function (x) { return !x.removable; });
    if (!disks.length) disks = sto.disks || [];
    var shown = disks.slice(0, 2), more = disks.length - shown.length;
    var h = '<div class="g2disks">' + (shown.length ? shown.map(function (x, i) {
      var p = x.phys || {}, pct = Math.max(0, Math.min(100, x.pct || 0));
      var col = pct >= 90 ? G2C.coral : pct >= 80 ? G2C.amber : G2C.blue;
      var name = [p.name || x.label].filter(Boolean).join('');
      return (i ? '<div class="g2dv"></div>' : '') + '<div class="g2dr" data-drive="' + esc(x.l) + ':\\" title="' + esc(name) + '">' +
        '<div class="row l1">' + g2ic('disk', 15) + '<b>' + esc(x.l) + ':</b><span class="nm">' + esc(name) + '</span><span class="sp"></span><span class="num"><b>' + gb(x.total - x.free) + '</b> <span class="tot">/ ' + gb(x.total) + '</span></span></div>' +
        '<div class="g2bar"><i style="width:' + pct + '%;background:' + col + '"></i></div>' +
        '<div class="row lbl num"><span>%' + pct + ' dolu</span><span class="sp"></span><span>' + (pct >= 90 ? 'Çok az yer kaldı' : pct >= 80 ? 'Az yer kaldı' : 'Yeterli') + '</span></div></div>';
    }).join('') : '<div class="sub" style="padding:10px 0">Disk bulunamadı</div>') +
      (more > 0 ? '<div class="g2dv"></div><div class="g2moredrv" id="g2-moredrv">+' + more + ' disk daha · tümü ›</div>' : '') + '</div>';
    var sc = sto.scan || {}, bin = sto.bin || {}, br = sc.browsers || [];
    var tu = sc.tempUser, ts = sc.tempSys, tmp = tu != null ? tu + (ts || 0) : null;
    var brs = br.reduce(function (a, x) { return a + (x.size || 0); }, 0);
    var total = (tmp || 0) + (bin.size > 0 ? bin.size : 0) + brs;
    var rows = [
      { k: 'temp', n: 'Geçici dosyalar', v: tmp != null ? gb(tmp) : '–' },
      { k: 'bin', n: 'Çöp kutusu' + (bin.count > 0 ? ' · ' + bin.count + ' öğe' : ''), v: bin.size != null && bin.size >= 0 ? gb(bin.size) : '–' },
      { k: 'browser', n: 'Tarayıcı önbelleği', v: br.length ? gb(brs) : (sc.at ? '0 MB' : '–') }
    ];
    h += '<div class="g2sh"><span>Temizlenebilir</span><span class="sp"></span><span class="num g2tot">' + gb(total) + '</span></div>' +
      '<div class="g2clean">' + rows.map(function (r) { return '<div class="kv" data-clean="' + r.k + '" title="Temizlemek için tıkla"><span>' + r.n + '</span><b>' + r.v + '</b></div>'; }).join('') + '</div>';
    h += '<div class="g2acts"><span class="g2btn pri big" id="g2-clean">' + g2ic('broom', 14) + ' Temizle</span><span class="g2btn big" id="g2-disks">Diskleri aç</span></div>';
    h += '<div class="g2foot"><span class="g2all" id="g2-all">Tüm araçlar ›</span></div>';
    G.innerHTML = h;
    on(G, '#g2-all', function () { setDetail(true); });
    on(G, '#g2-moredrv', function () { setDetail(true); });
    on(G, '#g2-disks', function () { act('thispc'); });
    each(G, '[data-drive]', function (el) { el.onclick = function () { act('open', { path: el.getAttribute('data-drive') }); }; });
    function on2(sel) { var e = $('pane-dep').querySelector(sel); if (e) e.click(); }
    on(G, '#g2-clean', function () {
      var boxes = '<label class="chk"><input type="checkbox" name="temp" checked> Geçici ve gereksiz dosyalar · ' + (tmp != null ? gb(tmp) : '–') + '</label>' +
        (br.length ? '<label class="chk"><input type="checkbox" name="browser" checked> Tarayıcı önbelleği · ' + gb(brs) + '</label>' : '') +
        (bin.count > 0 ? '<label class="chk"><input type="checkbox" name="bin"> Çöp kutusu · ' + gb(bin.size) + ' (kalıcı silinir)</label>' : '');
      confirmBox('Temizle', 'Temizlenecekleri seç. Geçici dosyalar, küçük resim ve güncelleme önbelleği ile hata raporları Windows tarafından yeniden oluşturulur; tarayıcıda sadece önbellek silinir (şifreler, çerezler kalır). Kişisel dosyalarına dokunulmaz.', 'Temizle', function (v) {
        if (v.temp) act('tempclean');
        if (v.browser && br.length) act('browserclean', { names: br.map(function (x) { return x.n; }).join(',') });
        if (v.bin) act('binempty');
        if (v.temp || v.browser || v.bin) toast('Temizleniyor…', 12000);
      }, true, boxes);
    });
    each(G, '[data-clean]', function (el) {
      el.onclick = function () { var k = el.getAttribute('data-clean'); if (k === 'temp') on2('#b-temp'); else if (k === 'bin') on2('#b-bin'); else if (k === 'browser') on2('#b-browser'); };
    });
  }

  function on(root, sel, f) { var e = root.querySelector(sel); if (e) e.addEventListener('click', f); }
  function each(root, sel, f) { Array.prototype.forEach.call(root.querySelectorAll(sel), f); }
  function statusLine() {
    if (!sec) { $('statusline').innerHTML = ''; return; }
    var n = sec.ded.length;
    $('statusline').innerHTML = '<span class="dot ' + (defOn() && fwOn() ? 'ok' : 'bad') + '"></span> ' + (defOn() && fwOn() ? 'Koruma açık' : 'Koruma eksik') +
      ' <span class="dot ' + (sec.score >= 80 ? 'ok' : sec.score >= 60 ? 'warn' : 'bad') + '"></span> Puan ' + sec.score + (n ? ' <span class="dot bad"></span> ' + n + ' uyarı' : '');
  }
  function render() {
    if (!$('modal').classList.contains('hide') && document.activeElement && document.activeElement.tagName === 'INPUT') return;
    if (document.activeElement && document.activeElement.id === 'pq') { renderProgs(); return; }
    var sy = window.scrollY, s1 = $('g2').scrollTop, s2 = $('detbody').scrollTop;
    renderCollapsed();
    // hotfix-1212: only the visible view is rebuilt (summary OR detail), and the two scroll areas keep their position
    if (cfg.expanded) { if (cfg.tab === 'guv') { if (detail) renderGuv(); else renderG2Guv(); } else { if (detail) renderDep(); else renderG2Dep(); } }
    window.scrollTo(0, sy);
    if ($('g2').scrollTop !== s1) $('g2').scrollTop = s1;
    if ($('detbody').scrollTop !== s2) $('detbody').scrollTop = s2;
  }

  // ---------------- USB toast
  var usbT;
  function showUsb(u) {
    var t = new Date(), hm = ('0' + t.getHours()).slice(-2) + ':' + ('0' + t.getMinutes()).slice(-2);
    $('usb').innerHTML = '<div class="ic"><svg viewBox="0 0 24 24"><path d="M8 7.5V4h3v3.5M11 4h3l2 3v3M10 8.5v3.2c0 3 1.4 5.3 4 6.8M10 14.5H7.5A1.5 1.5 0 0 1 6 13V10"/><circle cx="14.5" cy="11.5" r="1.1" fill="currentColor" stroke="none"/></svg></div>' +
      '<div><h4>USB aygıtı bağlandı</h4><p>' + esc(u.label || 'Çıkarılabilir disk') + (u.size ? ' ' + gb(u.size) : '') + '<br>' + esc(u.drive) + '\\ olarak tanındı · ' + hm +
      (u.autorun ? '<br><span class="badc">autorun.inf var: dikkat, otomatik çalıştırma dosyası</span>' : '') + (u.exes ? '<br><span class="warnc">Kökte ' + u.exes + ' program dosyası var</span>' : '') + '</p></div><span class="x" id="usbx">✕</span>';
    $('usb').classList.remove('hide'); $('usbx').onclick = function () { $('usb').classList.add('hide'); };
    clearTimeout(usbT); usbT = setTimeout(function () { $('usb').classList.add('hide'); }, 12000);
  }

  // ---------------- host messages
  // hotfix-1212: unchanged polls are ignored, and a rebuild never happens while the user is scrolling (it froze, then jumped)
  var lastSec = '', lastSto = '', lastScrollAt = 0, pendR = 0;
  ['g2', 'detbody'].forEach(function (id) { $(id).addEventListener('scroll', function () { lastScrollAt = Date.now(); }, { passive: true }); });
  function renderSoon() {
    var w = 900 - (Date.now() - lastScrollAt);
    if (w > 0) { if (!pendR) pendR = setTimeout(function () { pendR = 0; renderSoon(); }, w + 30); return; }
    render();
  }
  if (host) host.addEventListener('message', function (e) {
    var m = String(e.data), i = m.indexOf(':'), k = m.substr(0, i), v = m.substr(i + 1);
    try {
      if (k === 'cfg') { cfg = JSON.parse(v); layout(); }
      else if (k === 'sec') { if (v === lastSec) return; lastSec = v; sec = JSON.parse(v); renderSoon(); }
      else if (k === 'sto') { if (v === lastSto) return; lastSto = v; sto = JSON.parse(v); renderSoon(); }
      else if (k === 'toast') toast(v);
      else if (k === 'done') { var d = JSON.parse(v); toast(d.t, 8000); }
      else if (k === 'usb') showUsb(JSON.parse(v));
    } catch (err) { }
  });
  layout();
  post('ready');
})();
